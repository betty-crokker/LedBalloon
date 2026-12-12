using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using LedBalloon.Core.Models;

namespace LedBalloon.Core.Layout;

/// <summary>One scene in a playlist, and how long it is shown for.</summary>
public sealed class PlaylistStep
{
    [JsonPropertyName("scene")] public string SceneId { get; set; } = string.Empty;

    [JsonPropertyName("seconds")] public int Seconds { get; set; } = 600;
}

/// <summary>
/// Scenes shown one after another, each for its own time.
/// <para>
/// A playlist is not put on the house by itself: a scene says which controllers run one, so a timer
/// or the power-cut setting only ever has to name a scene. Each controller runs its own copy, with
/// the app closed, and shows its own part of every step.
/// </para>
/// </summary>
public sealed class Playlist
{
    /// <summary>The most entries WLED keeps of a playlist; it drops the rest without a word.</summary>
    public const int MostEntries = 100;

    /// <summary>
    /// The longest a step can be. WLED keeps the time in tenths of a second in 16 bits, which is 109
    /// minutes; this is the round number under it.
    /// </summary>
    public const int LongestSeconds = 105 * 60;

    /// <summary>The shortest a step can be.</summary>
    public const int ShortestSeconds = 5;

    [JsonPropertyName("id")] public string Id { get; set; } = Guid.NewGuid().ToString("n")[..8];

    [JsonPropertyName("name")] public string Name { get; set; } = "Playlist";

    [JsonPropertyName("steps")] public List<PlaylistStep> Steps { get; set; } = [];

    /// <summary>The fade from one scene to the next, in tenths of a second.</summary>
    [JsonPropertyName("fade")] public int Fade { get; set; } = 20;

    [JsonPropertyName("shuffle")] public bool Shuffle { get; set; }

    /// <summary>How many times to play it through; 0 plays it until something else is shown.</summary>
    [JsonPropertyName("times")] public int Times { get; set; }

    /// <summary>
    /// The scene shown once it has played <see cref="Times"/> times, or null to turn the lights off.
    /// </summary>
    [JsonPropertyName("endScene")] public string? EndSceneId { get; set; }

    /// <summary>True when it finishes by turning the lights off.</summary>
    [JsonIgnore] public bool EndsDark => Times > 0 && EndSceneId is null;

    /// <summary>True when this plays a scene, as a step or at the end.</summary>
    public bool Uses(string sceneId) =>
        Steps.Any(step => string.Equals(step.SceneId, sceneId, StringComparison.Ordinal)) ||
        (Times > 0 && string.Equals(EndSceneId, sceneId, StringComparison.Ordinal));

    public Playlist Clone() => new()
    {
        Id = Id,
        Name = Name,
        Steps = [.. Steps.Select(step => new PlaylistStep { SceneId = step.SceneId, Seconds = step.Seconds })],
        Fade = Fade,
        Shuffle = Shuffle,
        Times = Times,
        EndSceneId = EndSceneId,
    };

    public override string ToString() => Name;
}

/// <summary>Works out what a playlist means for one controller.</summary>
public static class PlaylistPlan
{
    /// <summary>The playlist a scene has this controller run, or null when it shows its own effects.</summary>
    public static Playlist? For(LedBalloonProject project, Scene scene, string controllerKey)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scene);

        return scene.Playlists.TryGetValue(controllerKey, out string? id) ? project.FindPlaylist(id) : null;
    }

    /// <summary>
    /// What one controller shows, in order: one entry per entry of the playlist, whichever
    /// controller it is.
    /// </summary>
    /// <remarks>
    /// A step whose scene says nothing about this controller repeats the scene before it, so the
    /// controller carries on as it was and changes again when the others do. Before the first such
    /// scene that is the last one, which is what it would be from the second time round.
    /// Empty when none of the scenes is about this controller.
    /// </remarks>
    public static IReadOnlyList<(Scene Scene, int Seconds)> On(
        LedBalloonProject project, Playlist playlist, string controllerKey)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(playlist);

        List<(Scene Scene, int Seconds)> order =
        [
            .. Order(playlist)
                .Select(step => (Scene: project.FindScene(step.SceneId), step.Seconds))
                .Where(step => step.Scene is { Playlists.Count: 0 })
                .Select(step => (step.Scene!, Math.Clamp(step.Seconds, Playlist.ShortestSeconds, Playlist.LongestSeconds))),
        ];

        Scene? showing = order.LastOrDefault(step => project.Covers(step.Scene, controllerKey)).Scene;

        if (showing is null)
        {
            return [];
        }

        var entries = new List<(Scene, int)>();

        foreach ((Scene scene, int seconds) in order)
        {
            showing = project.Covers(scene, controllerKey) ? scene : showing;
            entries.Add((showing, seconds));
        }

        return entries;
    }

    /// <summary>
    /// The playlist as a controller keeps it, or null when it has nothing to show there.
    /// </summary>
    /// <param name="slotOf">The preset slot that controller keeps a scene in.</param>
    /// <param name="offSlot">The slot of its "everything off" preset, for a playlist that ends dark.</param>
    public static WledPlaylist? Build(
        LedBalloonProject project,
        Playlist playlist,
        string controllerKey,
        Func<Scene, int?> slotOf,
        int? offSlot)
    {
        ArgumentNullException.ThrowIfNull(slotOf);

        List<(int Slot, int Seconds)> entries =
        [
            .. On(project, playlist, controllerKey)
                .Select(entry => (Slot: slotOf(entry.Scene), entry.Seconds))
                .Where(entry => entry.Slot is not null)
                .Select(entry => (entry.Slot!.Value, entry.Seconds)),
        ];

        if (entries.Count == 0)
        {
            return null;
        }

        // Nothing to go to when the last scene says nothing about this controller: it stays as it is.
        int? end = playlist.EndsDark ? offSlot
            : playlist.Times > 0 && project.FindScene(playlist.EndSceneId) is { Playlists.Count: 0 } last &&
              project.Covers(last, controllerKey) ? slotOf(last)
            : null;

        return new WledPlaylist
        {
            Presets = [.. entries.Select(entry => entry.Slot)],
            Durations = [.. entries.Select(entry => entry.Seconds * 10)],
            Transitions = [.. entries.Select(_ => Math.Max(playlist.Fade, 0))],
            Repeat = playlist.Times > 0 ? playlist.Times / Rounds(playlist) : 0,
            EndPreset = end ?? 0,
        };
    }

    /// <summary>
    /// How many times through the list is written out. More than one only when shuffling, so that
    /// the order is not the same every time round.
    /// </summary>
    private static int Rounds(Playlist playlist)
    {
        int room = playlist.Steps.Count == 0 ? 1 : Playlist.MostEntries / playlist.Steps.Count;

        if (!playlist.Shuffle || room < 2)
        {
            return 1;
        }

        // A number of times has to come out even, or it would stop part way through a round.
        return playlist.Times <= 0
            ? room
            : Enumerable.Range(1, Math.Min(room, playlist.Times)).Last(n => playlist.Times % n == 0);
    }

    /// <summary>The steps in the order they are played.</summary>
    /// <remarks>
    /// Shuffled here rather than by WLED, because every controller would shuffle by itself and the
    /// two sides of the house would show different scenes. The order follows from the playlist, so
    /// saving it twice writes the same thing.
    /// </remarks>
    internal static IReadOnlyList<PlaylistStep> Order(Playlist playlist)
    {
        if (!playlist.Shuffle)
        {
            return playlist.Steps;
        }

        string said = playlist.Id + string.Concat(playlist.Steps.Select(step => "|" + step.SceneId));
        var random = new Random(BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(said))));
        var order = new List<PlaylistStep>();

        for (int round = Rounds(playlist); round > 0; round--)
        {
            PlaylistStep[] next = [.. playlist.Steps];
            random.Shuffle(next);

            // Not the same scene twice running, where one round meets the next.
            if (next.Length > 1 && order.Count > 0 && next[0].SceneId == order[^1].SceneId)
            {
                (next[0], next[^1]) = (next[^1], next[0]);
            }

            order.AddRange(next);
        }

        return order;
    }
}