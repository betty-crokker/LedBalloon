using System.Text.Json.Nodes;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// A scene can have a controller run a playlist: other scenes, one after another. Each controller
/// keeps its own copy, as a WLED playlist inside the scene's preset, so these are about the copies
/// agreeing with each other and about what WLED will and will not do with one.
/// </summary>
public class AplaylistIsPublishedInsideAsceneTests
{
    private const string North = TestHouse.North;
    private const string South = TestHouse.South;

    private readonly LedBalloonProject _house = new()
    {
        Controllers = [new ControllerRef { Key = North, Name = "North" }, new ControllerRef { Key = South, Name = "South" }],
        Segments =
        [
            new Segment { Id = "stairs", Name = "Stairs", ControllerKey = North, Output = 1, Count = 48 },
            new Segment { Id = "roof", Name = "Roof", ControllerKey = South, Output = 1, Count = 20 },
        ],
    };

    private readonly Playlist _list = new() { Id = "evening", Name = "Holiday evening" };

    public AplaylistIsPublishedInsideAsceneTests()
    {
        _house.ReflowAll();
        _house.Playlists.Add(_list);
    }

    private Scene Step(string name, int seconds, byte? bright = 100, bool roof = true)
    {
        Scene scene = Add(name, bright, roof);
        _list.Steps.Add(new PlaylistStep { SceneId = scene.Id, Seconds = seconds });
        return scene;
    }

    private Scene Add(string name, byte? bright = 100, bool roof = true)
    {
        var scene = new Scene { Name = name, UnlistedSegmentsOff = false };
        scene.Segments["stairs"] = new SceneEntry { Effect = 1 };
        scene.SetBrightnessOn(North, bright);

        if (roof)
        {
            scene.Segments["roof"] = new SceneEntry { Effect = 2 };
            scene.SetBrightnessOn(South, bright);
        }

        _house.Scenes.Add(scene);
        return scene;
    }

    private Scene Running(params string[] controllers)
    {
        Scene scene = Add("Evening");
        foreach (string key in controllers)
        {
            scene.Playlists[key] = _list.Id;
        }

        return scene;
    }

    private static JsonObject Holding(params (int Slot, string Name)[] held)
    {
        var presets = new JsonObject();
        foreach ((int slot, string name) in held)
        {
            presets[$"{slot}"] = new JsonObject { ["n"] = name };
        }

        return presets;
    }

    [Fact]
    public void Each_controller_gets_its_own_slots_and_the_same_times()
    {
        Step("Christmas", 600);
        Step("Winter", 300);
        _list.Fade = 25;
        Scene evening = Running(North, South);

        WledPreset north = ScenePublisher.BuildFor(_house, evening, North, Holding((3, "Christmas"), (8, "Winter")));
        WledPreset south = ScenePublisher.BuildFor(_house, evening, South, Holding((5, "Winter"), (1, "Christmas")));

        Assert.Equal([3, 8], north.Playlist!.Presets!);
        Assert.Equal([1, 5], south.Playlist!.Presets!);
        Assert.Equal([6000, 3000], north.Playlist.Durations!);
        Assert.Equal(north.Playlist.Durations, south.Playlist.Durations);
        Assert.Equal([25, 25], north.Playlist.Transitions!);
        Assert.Equal(0, north.Playlist.Repeat);
    }

    [Fact]
    public void Only_the_controllers_told_to_run_it_do()
    {
        Step("Christmas", 600);
        Scene evening = Running(South);
        JsonObject held = Holding((1, "Christmas"));

        Assert.Null(ScenePublisher.BuildFor(_house, evening, North, held).Playlist);
        Assert.Equal(1, ScenePublisher.BuildFor(_house, evening, North, held).Segments![0].Effect);
        Assert.NotNull(ScenePublisher.BuildFor(_house, evening, South, held).Playlist);
    }

    /// <summary>WLED does not move a playlist along on a controller that is off.</summary>
    [Fact]
    public void It_comes_up_lit_with_its_first_scene_so_it_starts_on_a_dark_house()
    {
        Step("Christmas", 600, bright: 77);

        WledPreset preset = ScenePublisher.BuildFor(_house, Running(North), North, Holding((1, "Christmas")));

        Assert.True(preset.On);
        Assert.Equal((byte)77, preset.Brightness);
        Assert.Equal(1, preset.Segments![0].Effect);
    }

    /// <summary>And a step that switched the controller off would be the last it ever showed.</summary>
    [Fact]
    public void A_dark_step_is_every_segment_off_rather_than_the_controller_off()
    {
        Scene dark = Step("Dark", 600, bright: 0);

        WledPreset preset = ScenePublisher.BuildFor(_house, dark, North);

        Assert.True(preset.On);
        Assert.Null(preset.Brightness);
        Assert.All(preset.Segments!, segment => Assert.False(segment.On));

        _list.Steps.Clear();
        Assert.False(ScenePublisher.BuildFor(_house, dark, North).On);
    }

    [Fact]
    public void A_step_that_leaves_a_controller_alone_repeats_the_one_before_it()
    {
        Step("First", 60, roof: false);
        Step("Christmas", 600);
        Step("Stairs white", 300, roof: false);
        Scene evening = Running(North, South);

        WledPlaylist south = ScenePublisher
            .BuildFor(_house, evening, South, Holding((4, "Christmas"))).Playlist!;

        // The same changes at the same moments, with nothing to see at two of them.
        Assert.Equal([4, 4, 4], south.Presets!);
        Assert.Equal([600, 6000, 3000], south.Durations!);
    }

    [Fact]
    public void A_playlist_with_nothing_for_a_controller_leaves_it_alone()
    {
        Step("Stairs white", 300, roof: false);
        Scene evening = Running(North, South);

        Assert.False(_house.Covers(evening, South));
        Assert.True(_house.Covers(evening, North));
        Assert.Null(SceneResolver.ResolveFor(_house, evening, South).On);
    }

    [Fact]
    public void Shuffling_gives_every_controller_the_same_order_and_every_save_the_same_file()
    {
        for (int i = 0; i < 6; i++)
        {
            Step($"Scene {i}", 60);
        }

        _list.Shuffle = true;
        Scene evening = Running(North, South);
        JsonObject held = Holding([.. Enumerable.Range(0, 6).Select(i => (i + 1, $"Scene {i}"))]);

        int[] north = ScenePublisher.BuildFor(_house, evening, North, held).Playlist!.Presets!;

        Assert.Equal(north, ScenePublisher.BuildFor(_house, evening, South, held).Playlist!.Presets!);
        Assert.Equal(96, north.Length);
        Assert.All(north.Chunk(6), round => Assert.Equal([1, 2, 3, 4, 5, 6], round.Order()));
        Assert.True(north.Chunk(6).Select(round => string.Join(",", round)).Distinct().Count() > 1);
        Assert.All(north.Zip(north.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(37)]
    [InlineData(64)]
    public void A_number_of_times_comes_out_exact_when_shuffled(int times)
    {
        Step("A", 60);
        Step("B", 60);
        Step("C", 60);
        _list.Shuffle = true;
        _list.Times = times;

        WledPlaylist list = ScenePublisher
            .BuildFor(_house, Running(North), North, Holding((1, "A"), (2, "B"), (3, "C"))).Playlist!;

        Assert.Equal(times * 3, list.Presets!.Length * list.Repeat);
        Assert.True(list.Presets.Length <= Playlist.MostEntries);
    }

    [Fact]
    public void It_can_finish_on_a_scene_or_dark()
    {
        Step("Christmas", 600);
        Scene last = Add("Stairs white", roof: false);
        _list.Times = 2;
        _list.EndSceneId = last.Id;
        Scene evening = Running(North, South);
        JsonObject held = Holding((1, "Christmas"), (2, "Stairs white"), (9, TimedSwitch.OffName));

        Assert.Equal(2, ScenePublisher.BuildFor(_house, evening, North, held).Playlist!.EndPreset);

        // Nothing for this one to go to, so it stays where it is.
        Assert.Equal(0, ScenePublisher.BuildFor(_house, evening, South, held).Playlist!.EndPreset);

        _list.EndSceneId = null;
        Assert.Equal(9, ScenePublisher.BuildFor(_house, evening, North, held).Playlist!.EndPreset);
    }

    [Fact]
    public void A_scene_still_published_under_its_old_name_is_found()
    {
        Scene step = Step("Christmas", 600);
        step.PublishedAs = "Xmas";

        Assert.Equal(
            [7], ScenePublisher.BuildFor(_house, Running(North), North, Holding((7, "Xmas"))).Playlist!.Presets!);
    }

    [Fact]
    public async Task It_survives_being_saved_and_is_said_in_the_unsaved_list()
    {
        Step("Christmas", 600);
        Scene evening = Running();
        JsonObject before = ProjectChanges.Document(_house);
        evening.Playlists[North] = _list.Id;
        _list.Shuffle = true;

        IReadOnlyList<string> said = ProjectChanges.Describe(before, ProjectChanges.Document(_house));

        Assert.Contains("Playlist 'Holiday evening' changed", said);
        Assert.Contains("Scene 'Evening': North runs the playlist 'Holiday evening'", said);

        string path = Path.GetTempFileName();
        try
        {
            await ProjectStore.SaveAsync(_house, path);
            LedBalloonProject back = await ProjectStore.LoadAsync(path);

            Assert.Equal(_house.Fingerprint(), back.Fingerprint());
            Assert.NotNull(PlaylistPlan.For(back, back.FindScene(evening.Id)!, North));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Copying_a_scene_copies_what_its_controllers_run()
    {
        Scene evening = Running(North);
        var copy = new Scene();
        copy.CopyFrom(evening);
        copy.Playlists.Remove(North);

        Assert.Equal(_list.Id, evening.Clone().Playlists[North]);
    }
}