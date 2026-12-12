using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LedBalloon.Core.Layout;

namespace LedBalloon.App.ViewModels;

/// <summary>A scene a playlist can show.</summary>
/// <param name="LeavesOut">The controllers it says nothing about, in a sentence, or empty.</param>
public sealed record PlaylistScene(string Id, string Name, IBrush? Swatch, string LeavesOut)
{
    public override string ToString() => Name;
}

/// <summary>One scene in the playlist being edited, with how long it is up.</summary>
public sealed partial class PlaylistStepRow(IReadOnlyList<PlaylistScene> scenes, Action changed) : ObservableObject
{
    public IReadOnlyList<PlaylistScene> Scenes { get; } = scenes;

    [ObservableProperty] private int _number;
    [ObservableProperty] private PlaylistScene? _scene;

    /// <summary>In minutes, which is how anybody thinks of it. Fractions are allowed.</summary>
    [ObservableProperty] private decimal? _minutes = 10;

    public int Seconds => Math.Clamp(
        (int)Math.Round((Minutes ?? 1) * 60), Playlist.ShortestSeconds, Playlist.LongestSeconds);

    partial void OnMinutesChanged(decimal? value) => changed();
}

/// <summary>One playlist being edited.</summary>
public sealed partial class PlaylistDraft : ObservableObject
{
    public PlaylistDraft(Playlist playlist, IReadOnlyList<PlaylistScene> scenes)
    {
        ArgumentNullException.ThrowIfNull(playlist);

        Scenes = scenes;
        Id = playlist.Id;
        _name = playlist.Name;
        _fadeSeconds = playlist.Fade / 10m;
        _shuffle = playlist.Shuffle;
        _times = Math.Max(playlist.Times, 1);
        _ending = playlist.Times == 0 ? 0 : playlist.EndSceneId is null ? 2 : 1;
        _endScene = scenes.FirstOrDefault(scene => scene.Id == playlist.EndSceneId);

        foreach (PlaylistStep step in playlist.Steps)
        {
            Steps.Add(new PlaylistStepRow(scenes, Refresh)
            {
                Scene = scenes.FirstOrDefault(scene => scene.Id == step.SceneId),
                Minutes = Math.Round(step.Seconds / 60m, 2),
            });
        }

        Refresh();
    }

    public string Id { get; }

    public ObservableCollection<PlaylistStepRow> Steps { get; } = [];

    /// <summary>What there is to choose from, for a step and for the end.</summary>
    public IReadOnlyList<PlaylistScene> Scenes { get; }

    public IReadOnlyList<string> Endings { get; } =
    [
        "until something else is shown",
        "a number of times, then show a scene",
        "a number of times, then turn the lights off",
    ];

    [ObservableProperty] private string _name;
    [ObservableProperty] private decimal? _fadeSeconds;
    [ObservableProperty] private bool _shuffle;
    [ObservableProperty] private decimal? _times;
    [ObservableProperty] private PlaylistScene? _endScene;

    /// <summary>How long once through takes, in words.</summary>
    [ObservableProperty] private string _length = string.Empty;

    /// <summary>Which of <see cref="Endings"/> it is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Ends))]
    [NotifyPropertyChangedFor(nameof(EndsOnAscene))]
    private int _ending;

    /// <summary>True when it stops by itself, so there is a number of times to give.</summary>
    public bool Ends => Ending > 0;

    public bool EndsOnAscene => Ending == 1;

    /// <summary>What stops it being kept, or null.</summary>
    public string? Trouble =>
        string.IsNullOrWhiteSpace(Name) ? "Give the playlist a name."
        : Steps.Count == 0 ? $"'{Name}' has no scenes in it. Add one, or remove the playlist."
        : Steps.Any(step => step.Scene is null) ? $"Choose a scene for every line of '{Name}'."
        : EndsOnAscene && EndScene is null ? $"Choose the scene '{Name}' finishes on."
        : null;

    public bool CanAddStep => Steps.Count < Playlist.MostEntries;

    [RelayCommand(CanExecute = nameof(CanAddStep))]
    private void AddStep()
    {
        // The next scene not in it yet, and as long as the one before.
        Steps.Add(new PlaylistStepRow(Scenes, Refresh)
        {
            Scene = Scenes.FirstOrDefault(scene => Steps.All(step => step.Scene?.Id != scene.Id))
                    ?? Scenes.FirstOrDefault(),
            Minutes = Steps.LastOrDefault()?.Minutes ?? 10,
        });

        Refresh();
    }

    [RelayCommand]
    private void RemoveStep(PlaylistStepRow? step)
    {
        if (step is not null && Steps.Remove(step))
        {
            Refresh();
        }
    }

    [RelayCommand]
    private void MoveUp(PlaylistStepRow? step) => Move(step, -1);

    [RelayCommand]
    private void MoveDown(PlaylistStepRow? step) => Move(step, 1);

    private void Move(PlaylistStepRow? step, int by)
    {
        int at = step is null ? -1 : Steps.IndexOf(step);

        if (at >= 0 && at + by >= 0 && at + by < Steps.Count)
        {
            Steps.Move(at, at + by);
            Refresh();
        }
    }

    private void Refresh()
    {
        for (int i = 0; i < Steps.Count; i++)
        {
            Steps[i].Number = i + 1;
        }

        Length = Steps.Count == 0
            ? "Add the scenes to show, in order."
            : $"Once through takes {PlaylistsViewModel.Spoken(Steps.Sum(step => step.Seconds))}.";

        AddStepCommand.NotifyCanExecuteChanged();
    }

    /// <summary>This as it is kept. Only for one with no <see cref="Trouble"/>.</summary>
    public Playlist ToPlaylist() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        Steps = [.. Steps.Select(step => new PlaylistStep { SceneId = step.Scene!.Id, Seconds = step.Seconds })],
        Fade = (int)Math.Round((FadeSeconds ?? 0) * 10),
        Shuffle = Shuffle,
        Times = Ends ? (int)Math.Max(Times ?? 1, 1) : 0,
        EndSceneId = EndsOnAscene ? EndScene?.Id : null,
    };
}

/// <summary>
/// The playlists, open for editing. Works on copies, so closing the window any way but OK leaves
/// the project as it was.
/// </summary>
public sealed partial class PlaylistsViewModel : ObservableObject
{
    private readonly LedBalloonProject _project;
    private readonly IReadOnlyList<PlaylistScene> _scenes;

    public PlaylistsViewModel(LedBalloonProject project, string? openOn, Func<string, IBrush?> swatchFor)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(swatchFor);

        _project = project;

        // Not the ones that run a playlist themselves: WLED plays one at a time, and would leave this
        // one for the other and never come back.
        _scenes =
        [
            .. project.Scenes
                .Where(scene => scene.Playlists.Count == 0)
                .OrderBy(scene => scene.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(scene => new PlaylistScene(
                    scene.Id, scene.Name, swatchFor(scene.Name), LeftOutBy(scene))),
        ];

        foreach (Playlist playlist in project.Playlists
                     .OrderBy(list => list.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Playlists.Add(new PlaylistDraft(playlist, _scenes));
        }

        Selected = Playlists.FirstOrDefault(list => list.Id == openOn) ?? Playlists.FirstOrDefault();
    }

    private string LeftOutBy(Scene scene)
    {
        string[] missing =
        [
            .. _project.ActiveControllerKeys()
                .Where(key => !_project.Covers(scene, key))
                .Select(key => _project.FindController(key)?.Name ?? key),
        ];

        return missing.Length == 0
            ? string.Empty
            : $"Leaves out {string.Join(" and ", missing)}, which " +
              $"{(missing.Length == 1 ? "keeps" : "keep")} showing the scene before it.";
    }

    public ObservableCollection<PlaylistDraft> Playlists { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelected))]
    private PlaylistDraft? _selected;

    public bool HasSelected => Selected is not null;

    /// <summary>There has to be a scene before there can be a playlist of them.</summary>
    public bool HasScenes => _scenes.Count > 0;

    /// <summary>What has to be put right before this can be kept, or why something was refused.</summary>
    [ObservableProperty] private string _problem = string.Empty;

    /// <summary>The playlist to make a scene for once this is kept, when that was asked for.</summary>
    public string? MakeSceneFor { get; private set; }

    partial void OnSelectedChanged(PlaylistDraft? value) => Problem = string.Empty;

    [RelayCommand]
    private void NewPlaylist()
    {
        var draft = new PlaylistDraft(new Playlist { Name = Unique("New playlist", Playlists.Count) }, _scenes);
        Playlists.Add(draft);
        Selected = draft;
    }

    [RelayCommand]
    private void RemovePlaylist()
    {
        if (Selected is not { } draft)
        {
            return;
        }

        string[] running =
        [
            .. _project.Scenes
                .Where(scene => scene.Playlists.Values.Contains(draft.Id))
                .Select(scene => $"'{scene.Name}'"),
        ];

        if (running.Length > 0)
        {
            Problem = $"'{draft.Name}' cannot be removed while the scene{(running.Length == 1 ? "" : "s")} " +
                      $"{string.Join(" and ", running)} {(running.Length == 1 ? "runs" : "run")} it.";
            return;
        }

        Playlists.Remove(draft);
        Selected = Playlists.FirstOrDefault();
    }

    /// <summary>True when everything here can be kept. Otherwise says what cannot, and opens it.</summary>
    public bool Check()
    {
        if (Playlists.FirstOrDefault(list => list.Trouble is not null) is not { } wrong)
        {
            Problem = string.Empty;
            return true;
        }

        Selected = wrong;
        Problem = wrong.Trouble!;
        return false;
    }

    /// <summary>The same, and asks for a scene that plays the open one.</summary>
    public bool CheckAndMakeScene()
    {
        string? wanted = Selected?.Id;

        if (wanted is null || !Check())
        {
            return false;
        }

        MakeSceneFor = wanted;
        return true;
    }

    /// <summary>Puts what is here into the project.</summary>
    public void Keep()
    {
        // The later of two with one name gives way, so renaming one never renames another.
        for (int i = 0; i < Playlists.Count; i++)
        {
            Playlists[i].Name = Unique(Playlists[i].Name, i);
        }

        Dictionary<string, Playlist> kept = Playlists.ToDictionary(draft => draft.Id, draft => draft.ToPlaylist());

        // In the order they were, so opening the window and pressing OK changes nothing.
        _project.Playlists =
        [
            .. _project.Playlists.Where(list => kept.ContainsKey(list.Id)).Select(list => kept[list.Id]),
            .. kept.Values.Where(list => _project.FindPlaylist(list.Id) is null),
        ];
    }

    /// <summary>The name wanted, or the first with a number after it that none of the ones before has.</summary>
    private string Unique(string wanted, int before)
    {
        string name = wanted.Trim();

        for (int n = 2; Playlists.Take(before).Any(list =>
                 string.Equals(list.Name.Trim(), name, StringComparison.CurrentCultureIgnoreCase)); n++)
        {
            name = $"{wanted.Trim()} {n}";
        }

        return name;
    }

    /// <summary>A length of time in words: "10 minutes", "1 hour 5 minutes", "30 seconds".</summary>
    internal static string Spoken(int seconds)
    {
        var parts = new List<string>();

        void Say(int count, string unit)
        {
            if (count > 0)
            {
                parts.Add($"{count} {unit}{(count == 1 ? string.Empty : "s")}");
            }
        }

        Say(seconds / 3600, "hour");
        Say(seconds / 60 % 60, "minute");
        Say(seconds % 60, "second");

        return string.Join(" ", parts);
    }
}
