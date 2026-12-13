using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using LedBalloon.Core.Layout;

namespace LedBalloon.App.ViewModels;

/// <summary>
/// What the stretch editor is editing: this stretch's own settings, or a named look that other
/// stretches and scenes wear as well.
/// <para>
/// One or the other, chosen at the top of the window, because everything below it means something
/// different in each. A look used to be a picker underneath the effect and the colors, as though it
/// were one more of them, and changing anything on a stretch that wore one quietly stopped it
/// wearing it - while the words beside it said every other stretch would follow.
/// </para>
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Set between choosing "a named look" and saying which.</summary>
    private bool _choosingLook;

    /// <summary>The look the open stretch wears in the open scene, which is what edits then change.</summary>
    private Look? OpenLook => OpenEntry is { } entry ? Project.FindLook(entry.LookId) : null;

    /// <summary>Only for a stretch lit in an open scene: one that is dark wears nothing.</summary>
    public bool SegmentCanWearLook => SegmentHasSceneSwitch && SegmentLitInScene;

    public bool EditsOwnSettings
    {
        get => !EditsNamedLook;
        set
        {
            // The button that was let go says false; the one that was pressed says what is wanted.
            if (!value || EditsOwnSettings)
            {
                return;
            }

            _choosingLook = false;

            if (OpenLook is null)
            {
                RefreshLook();
                return;
            }

            ChangeWearing(entry => OwnSettings(entry));
        }
    }

    public bool EditsNamedLook
    {
        get => _choosingLook || OpenLook is not null;
        set
        {
            if (!value || EditsNamedLook)
            {
                return;
            }

            _choosingLook = true;
            RefreshLook();
        }
    }

    /// <summary>False while a look is being chosen, when there is nothing yet for an edit to be about.</summary>
    public bool SettingsCanChange => !_choosingLook;

    /// <summary>The look being edited. Choosing one puts it on the stretch.</summary>
    public LookRow? SegmentLook
    {
        get => OpenLook is { } look ? Looks.FirstOrDefault(row => ReferenceEquals(row.Look, look)) : null;
        set
        {
            if (value is null || ReferenceEquals(value.Look, OpenLook))
            {
                return;
            }

            _choosingLook = false;
            ChangeWearing(entry => WearLook(entry, value.Look));
        }
    }

    public bool HasSegmentLook => OpenLook is not null;

    public bool HasLooks => Looks.Count > 0;

    /// <summary>How far an edit made now reaches.</summary>
    public string EditReach
    {
        get
        {
            if (_choosingLook)
            {
                return HasLooks
                    ? "Choose the look to use here, or make a new one from this stretch's settings."
                    : "There are no looks yet. Make one from this stretch's settings, then use it on other stretches and in other scenes.";
            }

            if (OpenLook is not { } look)
            {
                return "Changes here affect only this stretch, in this scene.";
            }

            string[] others = [.. OthersWearing(look)];

            return others.Length switch
            {
                0 => $"You are editing the look \"{look.Name}\". Nothing else uses it yet.",
                <= 4 => $"You are editing the look \"{look.Name}\". Changes here also change {Listed(others)}.",
                _ => $"You are editing the look \"{look.Name}\". Changes here also change {string.Join(", ", others.Take(3))} " +
                     $"and {others.Length - 3} more.",
            };
        }
    }

    private static string Listed(string[] names) =>
        names.Length == 1 ? names[0] : $"{string.Join(", ", names[..^1])} and {names[^1]}";

    private IEnumerable<string> OthersWearing(Look look) =>
        from scene in Project.Scenes
        from run in Project.Segments
        where scene.Segments.TryGetValue(run.Id, out SceneEntry? entry) &&
              string.Equals(entry.LookId, look.Id, StringComparison.Ordinal) &&
              !ReferenceEquals(entry, OpenEntry)
        select $"{run.Name} in {scene.Name}";

    private void RefreshLook()
    {
        foreach (string name in (string[])
        [
            nameof(SegmentCanWearLook), nameof(EditsOwnSettings), nameof(EditsNamedLook),
            nameof(SettingsCanChange), nameof(SegmentLook), nameof(HasSegmentLook), nameof(HasLooks),
            nameof(EditReach),
        ])
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>Gives a scene's entry settings of its own, the same as the look it was wearing.</summary>
    private SceneEntry OwnSettings(SceneEntry entry)
    {
        if (entry.LookId is not null)
        {
            Project.Wearing(entry).CopyTo(entry);
            entry.LookId = null;
        }

        return entry;
    }

    private static void WearLook(SceneEntry entry, Look look)
    {
        // Cleared, so the reference is the only description of it.
        new Appearance().CopyTo(entry);
        entry.LookId = look.Id;
    }

    /// <summary>Changes whether the open stretch wears a look, and which.</summary>
    private void ChangeWearing(Action<SceneEntry> change)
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

        ReadTheSegmentAgain(0);
        change(entry);
        AfterWearingChanged(scene);
    }

    /// <summary>Every scene wearing a look is changed by an edit to it, and the way out names them.</summary>
    private void NoteLookEdited(Look look) =>
        _editedScenes.UnionWith(Project.Scenes
            .Where(scene => scene.Segments.Values.Any(entry =>
                string.Equals(entry.LookId, look.Id, StringComparison.Ordinal)))
            .Select(scene => scene.Id));

    /// <summary>Makes a look of what the stretch shows now, and puts it on the stretch.</summary>
    [RelayCommand]
    private async Task NewLookAsync()
    {
        if (SelectedSegment is not { } segment || Ask is not { } ask ||
            AppearanceOf(segment) is not { } appearance)
        {
            return;
        }

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: "Save as a look",
            Message: "It keeps this stretch's settings. This stretch uses the look from now on, and any " +
                     "other stretch or scene can too.",
            AcceptText: "Save",
            CancelText: "Cancel",
            InputLabel: "Look name",
            InputDefault: Project.UniqueLookName($"{segment.Name} look")));

        if (!answer.Accepted || answer.Input is not { Length: > 0 } name)
        {
            return;
        }

        var look = new Look { Name = Project.UniqueLookName(name) };
        appearance.CopyTo(look);
        look.On = null;
        Project.Looks.Add(look);

        _choosingLook = false;
        RebuildLooks();
        ChangeWearing(entry => WearLook(entry, look));
    }

    [RelayCommand]
    private async Task RenameLookAsync()
    {
        if (SegmentLook is not { } row || Ask is not { } ask)
        {
            return;
        }

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: $"Rename '{row.Name}'?",
            Message: "Everything that uses this look follows the new name.",
            AcceptText: "Rename",
            CancelText: "Cancel",
            InputLabel: "Look name",
            InputDefault: row.Name));

        if (answer.Accepted && answer.Input is { Length: > 0 } name)
        {
            row.Name = name;
            AfterProjectChanged($"The look is called '{row.Name}' now. Save to keep it.");
            RefreshLook();
        }
    }

    /// <summary>
    /// Removes a look, writing what it meant into everything wearing it first.
    /// <para>
    /// A dangling reference resolves to nothing, which would take those stretches dark. Nobody
    /// deleting a name means "and turn those off", so the description is inlined and the scenes go
    /// on looking exactly as they did - they simply stop following this name.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task DeleteLookAsync()
    {
        if (OpenLook is not { } look || SelectedScene?.Scene is not { } scene || Ask is not { } ask)
        {
            return;
        }

        string[] others = [.. OthersWearing(look)];

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: $"Delete the look '{look.Name}'?",
            Message: (others.Length == 0 ? "Only this stretch uses it. It keeps" : $"This stretch uses it, and so {(others.Length == 1 ? "does" : "do")} {Listed(others)}. They keep") +
                     " the same settings, but no longer change together.",
            AcceptText: "Delete",
            CancelText: "Keep it"));

        if (!answer.Accepted)
        {
            return;
        }

        NoteLookEdited(look);

        foreach (SceneEntry entry in Project.Scenes.SelectMany(each => each.Segments.Values)
                     .Where(entry => string.Equals(entry.LookId, look.Id, StringComparison.Ordinal)))
        {
            OwnSettings(entry);
        }

        Project.Looks.Remove(look);
        RebuildLooks();
        AfterWearingChanged(scene);
    }

    /// <summary>Every look, and everything wearing one, as it was when the editor opened.</summary>
    private sealed record LooksAsTheyWere(
        List<(Look Look, string Name, Appearance Said)> Looks,
        List<(SceneEntry Entry, string LookId)> Wearers);

    private LooksAsTheyWere RememberLooks() => new(
        [
            .. Project.Looks.Select(look =>
            {
                var said = new Appearance();
                look.CopyTo(said);
                return (look, look.Name, said);
            }),
        ],
        [
            .. Project.Scenes.SelectMany(scene => scene.Segments.Values)
                .Where(entry => entry.LookId is not null)
                .Select(entry => (entry, entry.LookId!)),
        ]);

    /// <summary>Cancel undoes what was done to the looks as well, wherever else they are worn.</summary>
    private void PutLooksBack(LooksAsTheyWere before)
    {
        Project.Looks.Clear();

        foreach ((Look look, string name, Appearance said) in before.Looks)
        {
            look.Name = name;
            said.CopyTo(look);
            Project.Looks.Add(look);
        }

        foreach ((SceneEntry entry, string lookId) in before.Wearers)
        {
            new Appearance().CopyTo(entry);
            entry.LookId = lookId;
        }

        RebuildLooks();
    }
}
