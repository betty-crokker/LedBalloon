using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;

namespace LedBalloon.App.ViewModels;

/// <summary>Playlists: making them, having a controller run one in a scene, and seeing it play.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Opens the playlists. Set by the window that can host a dialog. True for OK.</summary>
    public Func<PlaylistsViewModel, Task<bool>>? ShowPlaylists { get; set; }

    [RelayCommand]
    private Task OpenPlaylistsAsync() => EditPlaylistsAsync(null);

    /// <summary>Opens the playlists on one of them, and keeps what was changed on OK.</summary>
    private async Task EditPlaylistsAsync(string? openOn)
    {
        if (ShowPlaylists is not { } show)
        {
            return;
        }

        var editor = new PlaylistsViewModel(Project, openOn, SwatchFor);

        if (!await show(editor))
        {
            return;
        }

        JsonNode? before = LedBalloon.Core.Layout.ProjectChanges.Document(Project)["playlists"];
        editor.Keep();

        if (!JsonNode.DeepEquals(before, LedBalloon.Core.Layout.ProjectChanges.Document(Project)["playlists"]))
        {
            RedrawScene();
            AfterProjectChanged("Playlists changed. Save to put them on the controllers.");
        }

        if (editor.MakeSceneFor is { } wanted && Project.FindPlaylist(wanted) is { } playlist)
        {
            await NewScenePlayingAsync(playlist);
        }
    }

    /// <summary>A scene in which every controller runs this playlist, under a name asked for.</summary>
    private async Task NewScenePlayingAsync(Playlist playlist)
    {
        if (Ask is not { } ask)
        {
            return;
        }

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: "New scene",
            Message: $"Every controller runs '{playlist.Name}' in this scene. Timers can show it like any other.",
            AcceptText: "Create",
            CancelText: "Cancel",
            InputLabel: "Scene name",
            InputDefault: Project.UniqueSceneName(playlist.Name)));

        if (!answer.Accepted || answer.Input is not { Length: > 0 } name)
        {
            return;
        }

        var scene = new Scene { Name = Project.UniqueSceneName(name) };

        foreach (string key in Project.ActiveControllerKeys())
        {
            scene.Playlists[key] = playlist.Id;
        }

        AddNewScene(scene, $"'{scene.Name}' plays '{playlist.Name}'. Save to put it on the controllers.");
    }

    /// <summary>What the open scene has one controller do, for the choice at the head of its stretches.</summary>
    private ControllerPlaylist RunsOn(Scene scene, string key)
    {
        Playlist? running = PlaylistPlan.For(Project, scene, key);
        Playlist[] uses = [.. Project.Playlists.Where(list => list.Uses(scene.Id))];

        string note = string.Empty;

        if (running is not null)
        {
            string[] silent =
            [
                .. running.Steps
                    .Select(step => Project.FindScene(step.SceneId))
                    .Where(step => step is not null && !Project.Covers(step, key))
                    .Select(step => $"'{step!.Name}'")
                    .Distinct(),
            ];

            note = PlaylistPlan.On(Project, running, key).Count == 0
                ? $"None of its scenes say anything about {NameOf(key)}, so it is left as it was."
                : silent.Length > 0
                    ? $"{string.Join(" and ", silent)} {(silent.Length == 1 ? "leaves" : "leave")} {NameOf(key)} out, " +
                      $"so {NameOf(key)} keeps showing the scene before."
                    : string.Empty;
        }

        return new ControllerPlaylist(
            running,
            [.. Project.Playlists.OrderBy(list => list.Name, StringComparer.CurrentCultureIgnoreCase)],
            [
                .. (running?.Steps ?? []).Select((step, i) => new PlaylistLine(
                    i + 1,
                    Project.FindScene(step.SceneId)?.Name ?? "a scene that is gone",
                    PlaylistsViewModel.Spoken(step.Seconds),
                    Project.FindScene(step.SceneId) is { } shown ? SwatchFor(shown.Name) : null)),
            ],
            note,
            uses.Length == 0
                ? string.Empty
                : $"This scene is in the playlist '{uses[0].Name}', and a playlist cannot run another one.",
            chosen => _ = ChoosePlaylistAsync(key, chosen),
            () => EditPlaylistsAsync(running?.Id));
    }

    /// <summary>
    /// Has a controller run a playlist in the open scene, or show its own effects when given null.
    /// An empty id asks for a playlist to be made first.
    /// </summary>
    internal async Task ChoosePlaylistAsync(string key, string? id)
    {
        if (SelectedScene is not { Scene: { } scene })
        {
            return;
        }

        if (id is { Length: 0 })
        {
            await EditPlaylistsAsync(null);
            id = Project.Playlists.FirstOrDefault()?.Id;

            if (id is null || !ReferenceEquals(SelectedScene?.Scene, scene))
            {
                // Puts the choice back where it was. The window may also have left another scene open.
                RedrawScene();
                return;
            }
        }

        if (id is null)
        {
            scene.Playlists.Remove(key);
        }
        else
        {
            scene.Playlists[key] = id;
        }

        SceneEdited = true;
        _editedScenes.Add(scene.Id);

        OnSelectedSceneChanged(SelectedScene);
        AfterProjectChanged($"'{scene.Name}' changed. Save to put it on the controllers.");
    }

    private bool _redrawingScene;

    /// <summary>
    /// Describes the open scene again without sending it. What changed is a playlist, and the house
    /// may be busy with something that has nothing to do with the scene on screen.
    /// </summary>
    private void RedrawScene()
    {
        _redrawingScene = true;

        try
        {
            OnSelectedSceneChanged(SelectedScene);
        }
        finally
        {
            _redrawingScene = false;
        }
    }

    private string NameOf(string key) =>
        Project.FindController(key)?.Name ?? DeviceFor(key)?.DisplayName ?? key;

    // ---- Playing --------------------------------------------------------------------------------

    /// <summary>
    /// What to send one controller to put a scene on it: the scene itself; or, where it runs a
    /// playlist the controller already holds, the word to start it.
    /// </summary>
    /// <param name="unsaved">
    /// True when the controller does not hold that playlist as it is now, so it gets the first scene
    /// instead. A playlist names its scenes by slot, and they have none until they are saved.
    /// </param>
    private WledState StartingOrStopping(Scene scene, string key, WledState state, out bool unsaved)
    {
        unsaved = false;

        // Whatever was waiting to be sent may be the start of another playlist.
        if (_heldPatches.TryGetValue(key, out WledState? held))
        {
            held.Preset = null;
            held.PlaylistToRun = null;
        }

        if (PlaylistPlan.For(Project, scene, key) is not null)
        {
            if (HeldPlaylist(scene, key) is { } slot)
            {
                _heldPatches.Remove(key);
                return new WledState { Preset = slot };
            }

            unsaved = Project.Covers(scene, key);
        }

        // Said outright. WLED stops a playlist when it is sent an effect, and a scene that only
        // switches things off sends none - so the playlist would light them again at its next step.
        if (ControllerStates.TryGetValue(key, out WledState? now) && now.Playlist > 0 &&
            Project.Covers(scene, key))
        {
            state.PlaylistToRun = new WledPlaylist { Presets = [] };
        }

        return state;
    }

    /// <summary>The slot a controller holds a scene's playlist in, when it is the playlist as it is now.</summary>
    private int? HeldPlaylist(Scene scene, string key)
    {
        if (DeviceFor(key) is not { } device || PlaylistPlan.For(Project, scene, key) is not { } playlist ||
            device.Presets.FirstOrDefault(p => p.IsPlaylist && NamesScene(p.DisplayName, scene)) is not { } held)
        {
            return null;
        }

        WledPlaylist? wanted = PlaylistPlan.Build(
            Project,
            playlist,
            key,
            step => device.Presets.FirstOrDefault(p => NamesScene(p.DisplayName, step))?.Id,
            SlotOf(device, TimedSwitch.OffName));

        return wanted is not null && held.Playlist is { } has &&
               Same(wanted.Presets, has.Presets) && Same(wanted.Durations, has.Durations) &&
               Same(wanted.Transitions, has.Transitions) &&
               wanted.Repeat == (has.Repeat ?? 0) && wanted.EndPreset == (has.EndPreset ?? 0)
            ? held.Id
            : null;

        static bool Same(int[]? a, int[]? b) => (a ?? []).SequenceEqual(b ?? []);
    }

    /// <summary>
    /// Starts again, on every controller playing it, a playlist that a save just changed. WLED reads
    /// one when it starts and not again, so until then it plays the list as it was.
    /// </summary>
    private async Task RestartAsync(IReadOnlySet<Scene> changed)
    {
        foreach (DeviceViewModel device in Devices.ToList())
        {
            if (device.DeviceKey is { } key && ControllerStates.TryGetValue(key, out WledState? now) &&
                now.On == true && PlayingOn(key, now) is { } playing && changed.Contains(playing))
            {
                await device.Device.ApplyNowAsync(new WledState { Preset = now.Playlist });
            }
        }
    }

    private bool PlaylistIsWaiting(Scene scene) =>
        scene.Playlists.Keys.Any(key =>
            DeviceFor(key) is not null && Project.Covers(scene, key) && HeldPlaylist(scene, key) is null);

    private static string PlaylistNeedsSaving(Scene scene) =>
        $"'{scene.Name}' is showing the first scene of its playlist. Save, then show it again to start the playlist.";

    /// <summary>The scene whose playlist a controller is playing, or null when it is playing none of ours.</summary>
    private Scene? PlayingOn(string key, WledState now) =>
        now.Playlist is > 0 and { } slot &&
        DeviceFor(key)?.Presets.FirstOrDefault(p => p.Id == slot) is { } preset
            ? Project.Scenes.FirstOrDefault(scene =>
                scene.Playlists.ContainsKey(key) && NamesScene(preset.DisplayName, scene))
            : null;

    /// <summary>Which scene a playlist has got to, to follow the name of the one that runs it.</summary>
    private string StepBeingShown(Scene scene)
    {
        foreach (string key in scene.Playlists.Keys)
        {
            if (HouseStates.TryGetValue(key, out WledState? now) && now.Playlist > 0 && now.Preset is { } slot &&
                DeviceFor(key)?.Presets.FirstOrDefault(p => p.Id == slot) is { IsPlaylist: false } step)
            {
                return $", now at {step.DisplayName}";
            }
        }

        return string.Empty;
    }
}
