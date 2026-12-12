using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using LedBalloon.Core.Layout;

namespace LedBalloon.App.ViewModels;

/// <summary>One scene of a playlist, as a line to read.</summary>
public sealed record PlaylistLine(int Number, string Name, string Time, IBrush? Swatch);

/// <summary>
/// What one controller does in the open scene: show the effects listed under it, or run a playlist.
/// </summary>
public sealed partial class ControllerPlaylist(
    Playlist? running,
    IReadOnlyList<Playlist> offered,
    IReadOnlyList<PlaylistLine> steps,
    string note,
    string whyNot,
    Action<string?> choose,
    Func<Task> edit)
{
    /// <summary>The playlists there are to run, by name.</summary>
    public IReadOnlyList<Playlist> Offered { get; } = offered;

    /// <summary>What the playlist shows, in order, with how long each is up.</summary>
    public IReadOnlyList<PlaylistLine> Steps { get; } = steps;

    /// <summary>What is worth knowing about the playlist on this controller, or empty.</summary>
    public string Note { get; } = note;

    /// <summary>Why a playlist cannot be run here, or empty when it can.</summary>
    public string WhyNot { get; } = whyNot;

    public bool CanRun => WhyNot.Length == 0;

    /// <summary>Set when the choice is made; the row this belongs to is built again from the scene.</summary>
    public bool ShowsEffects
    {
        get => running is null;
        set
        {
            if (value && running is not null)
            {
                choose(null);
            }
        }
    }

    public bool RunsPlaylist
    {
        get => running is not null;
        set
        {
            if (value && running is null)
            {
                // With none to run yet, an empty id is asking for one to be made.
                choose(Offered.FirstOrDefault()?.Id ?? string.Empty);
            }
        }
    }

    public Playlist? Running
    {
        get => running;
        set
        {
            // Null is the box being taken off the screen, not somebody choosing nothing.
            if (value is not null && running is not null && value.Id != running.Id)
            {
                choose(value.Id);
            }
        }
    }

    [RelayCommand]
    private Task EditAsync() => edit();
}
